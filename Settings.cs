using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using Footlong;
using Footlong.Content;
using Footlong.PCG;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Math = System.Math;
using ConfigPage = Footlong.VendOS.ConfiguR.ConfiguR;

// RETUBED Co-op supplies the host's level size, because every PC builds the
// level itself. Zero means there is no shared size, so use the local setting.
internal static class StageSize
{
    internal static Func<int> Shared = null;
    internal static int Local(FacilityRun run, FacilityRun.StagePointer at) => FacilityShuffle.LocalSize(FacilityShuffle.LevelNumber(run, at));
}

public sealed partial class FacilityShuffle
{
    const int Step = 10, Stages = 6;

    sealed class StageControl
    {
        internal string page, label;
        internal int min, max, initial;
        internal ConfigEntry<int> setting;
        internal Slider row;
    }
    static readonly StageControl[] sizes = new StageControl[Stages], enemies = new StageControl[Stages];
    static bool syncing;
    float saveAt;

    void BindSettings()
    {
        Config.SaveOnConfigSet = false;
        for (int i = 0; i < Stages; ++i)
        {
            sizes[i] = Bind("Level size", "Shuffle: Size", i, 50, 200, 100,
                "Level size in percent. 100 is the game's own size for whichever map appears at this level.");
            enemies[i] = Bind("Enemies", "Shuffle: Enemies", i, 0, 400, 200,
                "Regular enemies in percent. 100 is the game's own number.");
        }
        Config.Save();
        ConfigPage.PortPagesRequested += AddSettings;
    }

    StageControl Bind(string section, string page, int stage, int min, int max, int initial, string help)
    {
        string label = $"Level {stage + 1} {(section == "Enemies" ? "enemies" : "size")} (%)";
        return new StageControl { page = page, label = label, min = min, max = max, initial = initial,
            setting = Config.Bind(section, $"Level {stage + 1} percent", initial,
                new ConfigDescription(help, new AcceptableValueRange<int>(min, max))) };
    }

    static int Snap(float value) => (int)Math.Round(value / Step) * Step;
    internal static int LocalSize(int stage) =>
        stage >= 0 && stage < Stages && sizes[stage] != null ? Snap(sizes[stage].setting.Value) : 100;

    void AddSettings(ConfigPage page)
    {
        AddPage(page, sizes);
        AddPage(page, enemies);
    }

    void AddPage(ConfigPage page, StageControl[] controls)
    {
        string key = Id + "." + controls[0].page;
        if (page.PortTabs.ContainsKey(key)) return;
        page.PortAddPage(key, controls[0].page);
        foreach (var control in controls)
        {
            var row = page.PortAddRow(key, page.PortFreeSliderPrefab);
            var slider = row.GetComponentInChildren<Slider>(true);
            slider.wholeNumbers = true;
            row.RoundToInt = true;
            row.SetOptions(control.label, control.min, control.max, () => Snap(control.setting.Value));
            slider.SetValueWithoutNotify(slider.value == control.min ? control.max : control.min);
            slider.value = Snap(control.setting.Value);
            control.row = slider;
            row.OnChange.AddListener(v => {
                if (syncing) return;
                control.setting.Value = Snap(v);
                Show(control);
                saveAt = Time.unscaledTime + .5f;
            });
        }
        var reset = page.PortAddRow(key, page.PortSettingButtonPrefab);
        reset.GetComponentInChildren<TMP_Text>(true).text = "Reset to defaults";
        reset.onClick.AddListener(() => {
            foreach (var control in controls) { control.setting.Value = control.initial; Show(control); }
            saveAt = Time.unscaledTime + .5f;
        });
        log.LogInfo($"{controls[0].page} settings page added.");
    }

    static void Show(StageControl control)
    {
        if (!control.row) return;
        syncing = true;
        try { control.row.value = control.setting.Value; }
        finally { syncing = false; }
    }

    void Update()
    {
        if (saveAt > 0 && Time.unscaledTime >= saveAt) SaveSettings();
    }

    void SaveSettings()
    {
        if (saveAt <= 0) return;
        saveAt = 0;
        Config.Save();
    }

    // Changes only this level's copy of the map settings. ResetStage puts them back.
    static void ApplySize(LevelLayoutCreator layout, int stage)
    {
        int shared = StageSize.Shared?.Invoke() ?? 0;
        int percent = shared > 0 ? shared : LocalSize(stage);
        if (percent < 50 || percent > 200) throw new InvalidOperationException("Invalid level size " + percent);
        log.LogInfo($"Level {stage + 1} size: {percent}%{(shared > 0 ? " from the co-op host" : "")}.");
        if (percent == 100) return;
        float size = percent / 100f;

        // More rooms do most of the growing, so hallways lengthen gently. Maps
        // already use few main rooms, so shrinking needs shorter hallways,
        // fewer bathrooms and fewer optional rooms.
        Change<float>(layout, "roomSpacing", v => v * (size > 1 ? Mathf.Min(Mathf.Sqrt(size), 1.3f) :
            layout is LevelLayoutCreatorHabs ? Mathf.Max(size, .7f) : size));
        if (layout is LevelLayoutCreatorBunkerFinale) return;
        Change<int>(layout, "supplyRoomCount", v => Count(v, size, 1));
        if (size < 1) FewerBathrooms(layout, size);
        switch (layout)
        {
            case LevelLayoutCreatorLoop: Change<int>(layout, "loopRoomCount", v => Count(v, size, 3)); break;
            case LevelLayoutCreatorLinear2Layer:
                // The second staircase joins room 2, so a single room drops both.
                Change<int>(layout, "linearRoomCount", v => Count(v, size, 1));
                if (Count(2, size, 1) < 2) Change<int[]>(layout, "connectionLocations", v => new int[0]);
                break;
            case LevelLayoutCreatorHabs: Change<int>(layout, "endRoomCount", v => Count(v, size, 1)); break;
            case LevelLayoutCreatorStilts:
                Change<int>(layout, "stiltRoomCount", v => Count(v, size, 1));
                if (size < 1)
                    foreach (var name in new[] { "startIntermediateRoomChance", "middleIntermediateRoomChance",
                        "endIntermediateRoomChance", "intermediateSupplyRoomChance" }) Change<float>(layout, name, v => v * size);
                break;
            case LevelLayoutCreatorSimpleBranch:
                // Reach lists its rooms one by one. Repeat the first pool on each side.
                int extra = Math.Max(0, (int)Math.Round(3 * (size - 1)));
                Change<ExternalReference<RoomPool>[]>(layout, "branchRoomPoolsRight", v => Repeat(v, (extra + 1) / 2));
                Change<ExternalReference<RoomPool>[]>(layout, "branchRoomPoolsLeft", v =>
                    size <= .6f ? new ExternalReference<RoomPool>[0] : Repeat(v, extra / 2));
                break;
        }
    }

    static void FewerBathrooms(LevelLayoutCreator layout, float size)
    {
        var generator = AccessTools.Field(layout.GetType(), "bathroomGenerator").GetValue(layout) as LevelLayoutUtils.BathroomGenerator;
        if (generator == null) return;
        float original = generator.bathroomSpacing;
        restore += () => generator.bathroomSpacing = original;
        generator.bathroomSpacing = original / (size * size);
    }
    static int Count(int value, float size, int least) =>
        value == 0 ? 0 : Math.Max(Math.Min(value, least), (int)Math.Round(value * size, MidpointRounding.AwayFromZero));

    static ExternalReference<RoomPool>[] Repeat(ExternalReference<RoomPool>[] pools, int extra)
    {
        if (extra == 0 || pools.Length == 0) return pools;
        var list = new List<ExternalReference<RoomPool>>(pools);
        for (int i = 0; i < extra; ++i) list.Insert(0, pools[0]);
        return list.ToArray();
    }

    static void Change<T>(LevelLayoutCreator layout, string name, Func<T, T> change)
    {
        var field = layout.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (field?.FieldType != typeof(T)) throw new InvalidOperationException("Map setting changed: " + name);
        var original = field.GetValue(layout);
        restore += () => field.SetValue(layout, original);
        field.SetValue(layout, change((T)original));
    }
}
