using System;
using System.Collections.Generic;
using System.Linq;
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

// RETUBED Co-op supplies the host's scale, because every PC builds the level
// itself. Zero means there is no shared scale, so use the local setting. The
// scale is an internal percentage: 100 is the map's own recipe.
internal static class StageSize
{
    internal static Func<int> Shared = null;
    internal static int Local(FacilityRun run, FacilityRun.StagePointer at) =>
        FacilityShuffle.ScaleFor(run.GetLevel(at)?.GetLevel()?.layout, FacilityShuffle.TargetArea(FacilityShuffle.LevelNumber(run, at)));
}
public sealed partial class FacilityShuffle
{
    const int Step = 10, Stages = 6;

    sealed class StageControl
    {
        internal string page, label;
        internal int min, max, initial;
        internal Func<float, int> snap;
        internal ConfigEntry<int> setting;
        internal Slider row;
    }
    static readonly StageControl[] sizes = new StageControl[Stages - 1], enemies = new StageControl[Stages];
    static bool syncing;
    float saveAt;

    void BindSettings()
    {
        Config.SaveOnConfigSet = false;
        for (int i = 0; i < sizes.Length; ++i)
            sizes[i] = Bind("Level size", $"Level {i + 1} percent", "Shuffle: Size", $"Level {i + 1} size (0 = normal, %)", -80, 200, 0, Snap,
                "How much smaller or larger than this level normally is, whichever map appears. 0 is the size of the map the game puts here.");
        for (int i = 0; i < Stages; ++i)
        {
            enemies[i] = Bind("Enemies", $"Level {i + 1} percent", "Shuffle: Enemies", $"Level {i + 1} enemies (%)", 0, 400, 200, Snap,
                "Regular enemies in percent. 100 is the game's own number.");
        }
        BindNpcs();
        BindToggles();
        Config.Save();
        ConfigPage.PortPagesRequested += AddSettings;
    }

    StageControl Bind(string section, string key, string page, string label, int min, int max, int initial, Func<float, int> snap, string help) =>
        new StageControl { page = page, label = label, min = min, max = max, initial = initial, snap = snap,
            setting = Config.Bind(section, key, initial, new ConfigDescription(help, new AcceptableValueRange<int>(min, max))) };

    static int Snap(float value) => (int)Math.Round(value / Step) * Step;

    // A level is as large as the map the game normally puts there. The Bridge
    // is always last and always the same size.
    internal static int TargetArea(int stage)
    {
        if (!On || stage < 0 || stage >= sizes.Length || sizes[stage] == null) return 0;
        int normal = measured[layouts[stage]].First(p => p.scale == 100).area;
        return (int)Math.Round(normal * (1 + Snap(sizes[stage].setting.Value) / 100f));
    }

    // Average walkable floor area measured in the game at each scale. Steps
    // are uneven because one more warehouse or Stilts platform is a big jump.
    // Smaller scales than these change nothing, and a larger Reach or Stilts
    // can cut off the way out.
    static readonly Dictionary<Type, (int scale, int area)[]> measured = new Dictionary<Type, (int, int)[]>
    {
        [typeof(LevelLayoutCreatorSimpleBranch)] = new[] { (50, 2020), (100, 2240), (110, 2900), (150, 3900), (200, 5650) },
        [typeof(LevelLayoutCreatorLoop)] = new[] { (50, 2900), (100, 2950), (150, 4130), (200, 4980), (300, 6150) },
        [typeof(LevelLayoutCreatorLinear2Layer)] = new[] { (50, 2680), (100, 4150), (120, 4300), (130, 5300), (200, 6700), (300, 9200) },
        [typeof(LevelLayoutCreatorHabs)] = new[] { (50, 3750), (100, 3830), (150, 4450), (200, 4950), (300, 6300) },
        [typeof(LevelLayoutCreatorStilts)] = new[] { (50, 3920), (100, 4380), (140, 4600), (150, 6300), (200, 6390) }
    };

    internal static int ScaleFor(LevelLayoutCreator layout, int area)
    {
        if (area <= 0 || layout == null || !measured.TryGetValue(layout.GetType(), out var points)) return 100;
        if (area <= points[0].area) return points[0].scale;
        for (int i = 1; i < points.Length; ++i)
        {
            var (low, high) = (points[i - 1], points[i]);
            if (area <= high.area)
                return Snap(low.scale + (high.scale - low.scale) * (area - low.area) / (float)(high.area - low.area));
        }
        return points[points.Length - 1].scale;
    }
    void AddSettings(ConfigPage page)
    {
        AddTogglePage(page);
        // The rest comes back with the page after the mod is on again.
        if (!On) return;
        AddPage(page, sizes);
        AddPage(page, enemies);
        AddPage(page, npcs);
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
            row.SetOptions(control.label, control.min, control.max, () => control.snap(control.setting.Value));
            slider.SetValueWithoutNotify(slider.value == control.min ? control.max : control.min);
            slider.value = control.snap(control.setting.Value);
            control.row = slider;
            row.OnChange.AddListener(v => {
                if (syncing) return;
                control.setting.Value = control.snap(v);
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
        int area = TargetArea(stage);
        int percent = shared > 0 ? shared : ScaleFor(layout, area);
        if (percent < 50 || percent > 300) throw new InvalidOperationException("Invalid level size " + percent);
        log.LogInfo($"Level {stage + 1} size: {percent}%{(shared > 0 ? " from the co-op host" : area > 0 ? $" for {area} m2" : "")}.");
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
                // The game gives every room pair its own staircase. Keep that, or
                // the way out can depend on crossing a room full of pits.
                int pairs = 0;
                Change<int>(layout, "linearRoomCount", v => pairs = Count(v, size, 1));
                Change<int[]>(layout, "connectionLocations", v => Enumerable.Range(1, pairs - 1).ToArray());
                break;
            case LevelLayoutCreatorHabs:
                // The hub is one huge room, so growing takes several more quarters.
                Change<int>(layout, "endRoomCount", v => v + Math.Max(0, (int)Math.Round(4 * (size - 1))));
                break;
            case LevelLayoutCreatorStilts:
                Change<int>(layout, "stiltRoomCount", v => Count(v, size, 1));
                if (size < 1)
                    foreach (var name in new[] { "startIntermediateRoomChance", "middleIntermediateRoomChance",
                        "endIntermediateRoomChance", "intermediateSupplyRoomChance" }) Change<float>(layout, name, v => v * size);
                break;
            case LevelLayoutCreatorSimpleBranch:
                // Reach lists its rooms one by one. Add combat rooms to both sides.
                int extra = Math.Max(0, (int)Math.Round(12 * (size - 1)));
                ExternalReference<RoomPool>[] right = null;
                Change<ExternalReference<RoomPool>[]>(layout, "branchRoomPoolsRight", v => { right = v; return Repeat(v, right, (extra + 1) / 2); });
                Change<ExternalReference<RoomPool>[]>(layout, "branchRoomPoolsLeft", v =>
                    size <= .6f ? new ExternalReference<RoomPool>[0] : Repeat(v, right, extra / 2));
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

    static ExternalReference<RoomPool>[] Repeat(ExternalReference<RoomPool>[] pools, ExternalReference<RoomPool>[] source, int extra)
    {
        if (extra == 0 || source.Length == 0) return pools;
        var list = new List<ExternalReference<RoomPool>>(pools);
        for (int i = 0; i < extra; ++i) list.Insert(0, source[0]);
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
