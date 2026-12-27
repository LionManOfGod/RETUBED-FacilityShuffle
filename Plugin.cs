using System;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Logging;
using Footlong;
using Footlong.Content;
using Footlong.PCG;
using Footlong.ProcGen;
using HarmonyLib;
using UnityEngine;
using UnityEngine.AI;
using Math = System.Math;
using ConfigPage = Footlong.VendOS.ConfiguR.ConfiguR;
using Rooms = Footlong.LevelLayoutUtils.EnemyEncounterGroup;
using Patrols = Footlong.LevelLayoutUtils.HallEnemies;

[BepInPlugin(Id, "Facility Shuffle", "1.18.1")]
[HarmonyPatch]
public sealed partial class FacilityShuffle : BaseUnityPlugin
{
    const string Id = "local.retubed.facilityshuffle";
    static ManualLogSource log;
    Harmony hooks;
    static Facility owner;
    static Action restore;
    static Encounters[] active;
    static readonly List<Batch> pending = new List<Batch>();
    static bool bridge;
        static bool waiting, ready;
    static Batch collecting;
    static readonly List<Vector3> occupied = new List<Vector3>();
    static int added, removed, skipped;
    static int enemyPercent = 100;

    void Awake()
    {
        log = Logger;
        BindSettings();
        hooks = new Harmony(Id);
        hooks.PatchAll(typeof(FacilityShuffle).Assembly);
        log.LogInfo("Facility Shuffle ready.");
    }

    void OnDestroy()
    {
        ConfigPage.PortPagesRequested -= AddSettings;
        SaveSettings();
        ResetStage();
        hooks?.UnpatchSelf();
    }

    static bool Eligible(FacilityRun run)
    {
        if (run?.config?.isMultiLevelRun != true || run.bakedCampaign?.Length != 1 ||
            run.bakedCampaign[0]?.levels?.Length != 6) return false;
        string mode = run.config.mode.RefId;
        return mode == "extref://footlong.base/FacilityGameMode/FGM_Campaign" ||
               mode == "extref://footlong.base/FacilityGameMode/FGM_FreePlay";
    }

    static readonly Type[] layouts = {
        typeof(LevelLayoutCreatorSimpleBranch), typeof(LevelLayoutCreatorLoop),
        typeof(LevelLayoutCreatorLinear2Layer), typeof(LevelLayoutCreatorHabs),
        typeof(LevelLayoutCreatorStilts), typeof(LevelLayoutCreatorBunkerFinale)
    };

    // Resolve difficulty from the maps saved in the run, including Infected Reach.
    static FacilityLevel[] Profiles(FacilityRun.Level[] slots)
    {
        var profiles = new FacilityLevel[6];
        foreach (var slot in slots)
        {
            var map = slot?.GetLevel();
            int i = Array.IndexOf(layouts, map?.layout?.GetType());
            if (i < 0 || profiles[i] != null) throw new InvalidOperationException("Unexpected Bunker layout");
            profiles[i] = map;
        }
        return profiles;
    }

    [HarmonyPostfix, HarmonyPatch(typeof(Facility), nameof(Facility.StartRun))]
    static void Shuffle()
    {
        try
        {
            var run = Facility.Run;
            if (!Eligible(run)) return;
            if ((Toggles.Current() & Toggles.Route) != 0)
            {
                log.LogInfo($"Seed {run.seed}: map order not shuffled.");
                return;
            }
            var slots = run.bakedCampaign[0].levels;
            var profiles = Profiles(slots);
            int[] order = Route.Order(run.seed);
            for (int i = 0; i < slots.Length; ++i)
            {
                if (profiles[i] != slots[i].GetLevel()) return;
                // Validate all source fields before changing the route.
                if (order[i] != i) ReadEncounters(profiles[i].layout);
            }
            var maps = slots.Select(slot => slot.level).ToArray();
            for (int i = 0; i < slots.Length; ++i) slots[i].level = maps[order[i]];
            log.LogInfo($"Seed {run.seed}: " + string.Join(" -> ", order.Select(i => profiles[i].displayName)));
        }
        catch (Exception ex) { log.LogError(ex); }
    }

    sealed class Encounters
    {
        internal Rooms rooms;
        internal Patrols halls;
        internal Encounters(LevelLayoutCreator layout, string roomsField, string hallsField)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            rooms = (Rooms)layout.GetType().GetField(roomsField, flags).GetValue(layout);
            halls = (Patrols)layout.GetType().GetField(hallsField, flags).GetValue(layout);
            if (rooms == null || halls.enemies == null) throw new InvalidOperationException("Empty encounter settings");
        }
    }

    static Encounters[] ReadEncounters(LevelLayoutCreator layout)
    {
        if (layout is LevelLayoutCreatorHabs)
            return new[] { new Encounters(layout,"roomEnemiesUpper","hallEnemiesUpper"),
                           new Encounters(layout,"roomEnemiesLower","hallEnemiesLower") };
        // Warehouses spawns its boss separately through the layout's bossSquad.
        string field = layout switch
        {
            LevelLayoutCreatorLinear2Layer => "enemyEncounters",
            LevelLayoutCreatorStilts => "intermediateRoomEnemies",
            _ => "roomEnemies"
        };
        return new[] { new Encounters(layout, field, "hallEnemies") };
    }

    static readonly string[] lootTables = {
        "FLT_Level1", "FLT_Level2", "FLT_Level3_v2", "FLT_Level4_v2", "FLT_Level5_v2"
    };

    // The coin exit points at stage index 2 even when the second map was skipped.
    static int LootTier(int stage) => System.Math.Min(stage + 1, lootTables.Length);
    // The last level before the Bridge has a quarter more.
    static float LootAmount(int stage) => stage >= lootTables.Length - 1 ? 1.25f : 1;

    static FieldInfo StartPool(LevelLayoutCreator layout)
    {
        return layout.GetType().GetField("startRoomPool", BindingFlags.NonPublic | BindingFlags.Instance);
    }

    static void SetEntrance(LevelLayoutCreator map, LevelLayoutCreator source)
    {
        // Only Reach has the giant bridge. Give it a regular entrance later in
        // the route so the coin exit cannot send players backwards or to itself.
        if ((map is LevelLayoutCreatorSimpleBranch) == (source is LevelLayoutCreatorSimpleBranch)) return;
        var field = StartPool(map);
        var original = field.GetValue(map);
        var replacement = StartPool(source).GetValue(source);
        restore += () => field.SetValue(map, original);
        field.SetValue(map, replacement);
    }

    // Check both permanent sources used by the hub item spawner, never the
    // temporary contents of a field machine or a CHIP still in the backpack.
    static HashSet<string> KnownBlueprints()
    {
        var profile = SaveManager.CurrentProfile;
        var xp = Singleton<ExperienceManager>.I;
        if (profile == null || !xp || !xp.levelUpRewards)
            throw new InvalidOperationException("Profile or level rewards unavailable");
        var known = new HashSet<string>(StringComparer.Ordinal);
        if (profile.TryGetComponent<Footlong.VendOS.VendOS.VendOsSaveData>("footlong.base", "VendOS", out var save))
            foreach (var id in save.UploadedItems) known.Add(id.RefId);
        foreach (var item in xp.levelUpRewards.GetTotalItemsForLevel(ExperienceManager.GetCurrentLevel()))
            if (item) known.Add(item.RefId.RefId);
        return known;
    }

    static bool Missing(HashSet<string> known, string id) =>
        !string.IsNullOrEmpty(id) && id != "extref://footlong.base/Item/AmmoBox" && !known.Contains(id);

    // If rolls keep missing the last unlock, search the current table directly.
    static IEnumerable<ItemDef> MachinePool(FacilityLootTableDef table)
    {
        foreach (var entry in table.Entries)
        {
            if (entry.Incidence <= 0 || entry.LootClass != LootClass.VendO) continue;
            if (entry.Loot is ItemDef item) yield return item;
            else if (entry.Loot is LootTable group)
            {
                foreach (var row in group.loot)
                    if (row.weight > 0 && row.asset.GetAsset() is ItemDef value) yield return value;
            }
            else if (entry.Loot is LootPatternDef pattern && entry.ItemSource is ItemFilterDef filter)
            {
                if (pattern.RefId.ObjectPath.EndsWith("/LP_SoloItem", StringComparison.Ordinal))
                {
                    foreach (var value in filter.GetFilteredItems()) yield return value;
                }
                else if (equipment != null)
                {
                    foreach (var value in equipment.BlueprintItems()) yield return value;
                }
            }
        }
    }

    // Track the original one alarm per VendO without locking the other sockets.
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vendo, object> alertedMachines =
        new System.Runtime.CompilerServices.ConditionalWeakTable<Vendo, object>();

    [HarmonyPrefix, HarmonyPatch(typeof(Vendo), "UpdateChips")]
    static void AllowChipRemoval(Vendo __instance, ref bool __0)
    {
        if (!__0) return;
        var facility = Singleton<Facility>.I;
        if (!facility || facility.State != Facility.GameState.Playing) return;
        var security = Singleton<SecuritySystem>.I;
        if (!security) return;
        // The game locks the machine and sounds the alarm itself.
        if (Off(Toggles.KeepTaking)) return;

        // The non-removal branch still refreshes AttachedCHIPs and the UI.
        __0 = false;
        if (alertedMachines.TryGetValue(__instance, out _)) return;
        alertedMachines.Add(__instance, new object());
        security.Alert(__instance.transform.position);
    }

    [HarmonyPrefix, HarmonyPatch(typeof(LevelLayoutUtils.VendoSpawner), "SpawnAt")]
    static bool StockMachine(VendOPoint __0, FacilityLootTableDef __1, LootBudget __2,
                             int __3, ExternalReference<ItemDef> ___vendo)
    {
        if (Off(Toggles.Blueprints) || !__0 || __0.Occupied || !__1 || __2 == null) return true;
        var run = Facility.Run;
        string mode = run?.config?.mode.RefId;
        if (mode != "extref://footlong.base/FacilityGameMode/FGM_Campaign" &&
            mode != "extref://footlong.base/FacilityGameMode/FGM_FreePlay") return true;
        try
        {
            var machine = __0.SpawnVendo(___vendo.GetAsset());
            var known = KnownBlueprints();
            var rng = new System.Random(__3);
            var choices = new List<ItemDef>();
            int remaining = __2.RemainingBudget;
            void Offer(ItemDef item)
            {
                if (!item || !Missing(known, item.RefId.RefId) || choices.Contains(item)) return;
                int cost = new LootItem(item).MaterialCost;
                if (cost > remaining) return;
                choices.Add(item);
                remaining -= cost;
            }
            // Roll with the game's weights. Rejected bundles don't consume room loot.
            for (int attempt = 0; attempt < 16 && choices.Count == 0; ++attempt)
            {
                var entry = __1.GetLootEntry(LootClass.VendO, rng);
                if (entry?.Loot == null) break;
                var ctx = new LootGenerationContext(rng.Next()) {
                    MaterialBudgetTotal = remaining,
                    MaterialBudgetTarget = (int)(entry.BudgetMultiplier * __2.BaseBudgetValue),
                    OverrideItemsSource = entry.ItemSource
                };
                entry.Loot.GenerateLoot(ctx);
                foreach (var drop in ctx.GeneratedLoot)
                {
                    Offer(drop.ItemDef);
                    if (drop.FillRound) Offer(drop.FillRound.Item);
                }
            }
            if (choices.Count == 0)
            {
                var pool = MachinePool(__1).Where(i => i && Missing(known, i.RefId.RefId) &&
                    new LootItem(i).MaterialCost <= remaining).Distinct().ToList();
                if (pool.Count > 0) Offer(pool[rng.Next(pool.Count)]);
            }
            if (choices.Count == 0)
            {
                log.LogInfo("VendO: no affordable missing blueprint in this pool.");
                return false;
            }
            int ports = System.Math.Min(choices.Count, rng.Next(3, 5));
            for (int i = 0; i < ports; ++i)
            {
                var chip = machine.SpawnChip();
                if (!chip) break;
                for (int j = i; j < choices.Count; j += ports)
                {
                    chip.StoredItems.Add(choices[j]);
                    __2.RemainingBudget -= new LootItem(choices[j]).MaterialCost;
                }
            }
        }
        catch (Exception ex)
        {
            log.LogError(ex);
            // Never try to place another machine on an occupied point.
            return !__0.Occupied;
        }
        return false;
    }

    // Habs has no field machines, only the empty one at the way out. Fill every
    // port with new blueprints. The level calls this once its rooms stand.
    [HarmonyPrefix, HarmonyPatch(typeof(LevelLayoutUtils.VendoSpawner), "Spawn")]
    static void FillHabsMachine(int __2)
    {
        if (Off(Toggles.Blueprints) || !owner || !waiting ||
            !(Facility.Run?.GetCurrentLevel()?.GetLevel()?.layout is LevelLayoutCreatorHabs)) return;
        try
        {
            var known = KnownBlueprints();
            var rng = new System.Random(__2);
            var fresh = ItemDb.GetAllItems().Where(i => i && Missing(known, i.RefId.RefId) &&
                i.TryGetProperty<ItemVendableDef>(out _) && i.TryGetProperty<ItemSpawnerDef>(out var spawner) && !spawner.IsHidden &&
                i.TryGetProperty<ItemLootDef>(out var loot) && loot.Incidence > 0)
                .Distinct().OrderBy(i => i.RefId.RefId, StringComparer.Ordinal).ToList();
            foreach (var machine in UnityEngine.Object.FindObjectsByType<Vendo>(FindObjectsSortMode.None).OrderBy(m => m.transform.position.sqrMagnitude))
            {
                int ports = ((CHIPSocket[])chipSockets.GetValue(machine)).Length, chips = 0, items = 0;
                for (; chips < ports && fresh.Count > 0; ++chips)
                {
                    var chip = machine.SpawnChip();
                    if (!chip) break;
                    // Leave something for the other ports when little is missing.
                    for (int n = Math.Min(3, (fresh.Count + ports - chips - 1) / (ports - chips)); n > 0; --n, ++items)
                    {
                        int pick = rng.Next(fresh.Count);
                        chip.StoredItems.Add(fresh[pick]);
                        fresh.RemoveAt(pick);
                    }
                }
                log.LogInfo($"Habs machine: {items} new blueprints on {chips} of {ports} chips, {fresh.Count} left.");
            }
        }
        catch (Exception ex) { log.LogError(ex); }
    }

    static TierLoot equipment;

    [HarmonyPrefix, HarmonyPatch(typeof(LootPatternDef), nameof(LootPatternDef.GenerateLoot))]
    static bool RollEquipment(LootPatternDef __instance, LootGenerationContext __0)
    {
        if (equipment == null || !equipment.Matches(__instance, __0, out bool ammo)) return true;
        try { return !equipment.Generate(__instance, __0, ammo); }
        catch (Exception ex) { log.LogError(ex); }
        return false;
    }

    // Replace the final, weather-adjusted roll without changing shared map assets.
    [HarmonyPatch]
    static class OrderedLoot
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            foreach (var layout in layouts)
                if (layout != typeof(LevelLayoutCreatorBunkerFinale))
                    yield return layout.GetMethod(nameof(LevelLayoutCreator.PostGenerateLevel),
                        BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        }

        static void Prefix(LevelLayoutCreator __instance, ref FacilityLootTableDef __1, ref LootBudget __2)
        {
            try
            {
                var run = Facility.Run;
                if (Off(Toggles.Loot) || !Eligible(run) || !ReferenceEquals(run.GetCurrentLevel()?.GetLevel()?.layout, __instance)) return;
                int tier = LootTier(run.currentStage.stage);
                string key = "extref://footlong.base/FacilityLootTable/" + lootTables[tier - 1];
                if (!ExternalReference<FacilityLootTableDef>.TryCreate(key, out var id) ||
                    !id.TryGetAsset(out var table))
                {
                    log.LogWarning($"Missing {key}, keeping original loot.");
                    return;
                }
                float amount = LootAmount(run.currentStage.stage);
                __2 = new LootBudget { RemainingBudget = (int)(table.TotalBudget * amount), BaseBudgetValue = (int)(table.BaseBudgetValue * amount) };
                __1 = table;
                equipment = new TierLoot(table, tier) { roomTable = table, roomBudget = __2, roomSeed = run.seed };
                log.LogInfo($"Loot tier {tier}: {key}, {equipment}");
            }
            catch (Exception ex) { log.LogError(ex); }
        }
    }

    // Outside a shuffled route, a map counts as its usual level number.
    internal static int LevelNumber(FacilityRun run, FacilityRun.StagePointer at) => Eligible(run) ? at.stage :
        Array.IndexOf(layouts, run.GetLevel(at)?.GetLevel()?.layout?.GetType());

    static void ResetStage()
    {
        equipment = null;
        standaloneRooms = null;
        pending.Clear();
        waiting = ready = false;
        bridge = false;
        collecting = null;
        occupied.Clear();
        added = removed = skipped = 0;
        active = null;
        off = 0;
        owner = null;
        restore?.Invoke();
        restore = null;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(Facility), "Start")]
    static void Begin(Facility __instance)
    {
        ResetStage();
        try
        {
            var run = Facility.Run;
            if (run?.config == null) return;
            off = Toggles.Current();
            if (off != 0) log.LogInfo("Options turned off: " + string.Join(", ", toggles.Where(t => Off(t.bit)).Select(t => t.label)) + ".");
            string mode = run.config.mode.RefId;
            if (mode != "extref://footlong.base/FacilityGameMode/FGM_Campaign" &&
                mode != "extref://footlong.base/FacilityGameMode/FGM_FreePlay") return;
            var current = run.GetCurrentLevel()?.GetLevel();
            if (!current || current.layout == null || !layouts.Contains(current.layout.GetType())) return;
            owner = __instance;
            bridge = current.layout is LevelLayoutCreatorBunkerFinale;
            waiting = true;
            bool eligible = Eligible(run);
            int stage = LevelNumber(run, run.currentStage);
            enemyPercent = On ? Snap(multiplier.setting.Value) : 100;
            // The hardest level, whichever map it is.
            if (On && stage == 4) enemyPercent = enemyPercent * 3 / 2;
            log.LogInfo($"Level {stage + 1}: {current.displayName}, enemies {enemyPercent}%.");
            ApplySize(current.layout, stage);
            if (!eligible) return;
            var slots = run.bakedCampaign[0].levels;
            var profiles = Profiles(slots);
            bool Matches(int[] order)
            {
                for (int i = 0; i < slots.Length; ++i)
                    if (slots[i].GetLevel() != profiles[order[i]]) return false;
                return true;
            }
            if (!Matches(Route.Order(run.seed)) && !Matches(Route.LegacyOrder(run.seed))) return;
            var map = slots[stage].GetLevel();
            var source = profiles[stage];
            if (map == source) return;
            SetEntrance(map.layout, source.layout);
            if (Off(Toggles.Difficulty))
            {
                log.LogInfo($"Stage {stage+1}: {map.displayName} with its own encounters.");
                return;
            }
            active = ReadEncounters(source.layout);
            // Facility and its repopulation coroutine read the same shared asset.
            var fields = new[] {
                nameof(map.alertResponseSosigs), nameof(map.alertResponseTeam),
                nameof(map.firstAlertResponderCount), nameof(map.maxAlertResponderCount),
                nameof(map.repopulate), nameof(map.repopulateStartTime),
                nameof(map.repopulateStartPeriod), nameof(map.repopulateSpeedupDuration),
                nameof(map.repopulateReplacePool), nameof(map.repopulateReplaceTeam)
            }.Select(n => typeof(FacilityLevel).GetField(n)).ToArray();
            var original = fields.Select(f => f.GetValue(map)).ToArray();
            restore += () => {
                for (int i = 0; i < fields.Length; ++i) fields[i].SetValue(map, original[i]);
            };
            foreach (var field in fields) field.SetValue(map, field.GetValue(source));
            log.LogInfo($"Stage {stage+1}: {map.displayName} with {source.displayName} encounters.");
        }
        catch (Exception ex) { ResetStage(); log.LogError(ex); }
    }

    [HarmonyPrefix, HarmonyPatch(typeof(Facility), "OnDestroy")]
    static void End(Facility __instance)
    {
        if (ReferenceEquals(owner, __instance)) ResetStage();
    }

    // Habs uses two populations. On other maps, mix them by room and patrol seed.
    [HarmonyPrefix, HarmonyPatch(typeof(LevelLayoutUtils), "SpawnEnemyEncounter",
        new Type[] { typeof(Rooms), typeof(RoomPlan), typeof(bool), typeof(GeneratedLevel), typeof(int) })]
    static void Room(ref Rooms __0, int __4)
    {
        if (active != null && __0 != null) __0 = active[__4 & (active.Length - 1)].rooms;
    }

    [HarmonyPrefix, HarmonyPatch(typeof(LevelLayoutUtils), "SpawnHallPatrol")]
    static void Hall(ref Patrols __2, int __3)
    {
        if (active != null) __2 = active[__3 & (active.Length - 1)].halls;
    }

    sealed class Batch
    {
        internal GeneratedLevel level;
        internal int first, end, seed;
        internal readonly List<(Weenie unit, ItemDef item)> drones = new List<(Weenie, ItemDef)>();
    }

    // Capture only the enemies the game actually generated, after its probability
    // rolls and room capacity limits. Both calls finish synchronously.
    [HarmonyPatch]
    static class RegularEncounters
    {
        static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(LevelLayoutUtils), "SpawnEnemyEncounter",
                new Type[] { typeof(Rooms), typeof(RoomPlan), typeof(bool), typeof(GeneratedLevel), typeof(int) });
            // Stilts platforms call this overload directly.
            yield return AccessTools.Method(typeof(LevelLayoutUtils), "SpawnEnemyEncounter",
                new Type[] { typeof(Rooms), typeof(GameObject), typeof(float), typeof(bool), typeof(GeneratedLevel), typeof(int) });
            yield return AccessTools.Method(typeof(LevelLayoutUtils), "SpawnHallPatrol");
        }

        static void Prefix(GeneratedLevel level, int seed, out Batch __state)
        {
            __state = null;
            if (!waiting || level?.sosigs == null || collecting != null) return;
            collecting = __state = new Batch { level = level, first = level.sosigs.Count, seed = seed };
        }

        static void Postfix(Batch __state)
        {
            if (__state == null) return;
            collecting = null;
            __state.end = __state.level.sosigs.Count;
            if (__state.end > __state.first || __state.drones.Count > 0) pending.Add(__state);
        }

        static void Finalizer(Batch __state)
        {
            if (__state != null) collecting = null;
        }
    }

    [HarmonyPostfix, HarmonyPatch(typeof(Items), "SpawnItem",
        new Type[] { typeof(ItemDef), typeof(Vector3), typeof(Quaternion) })]
    static void CaptureWeenie(ItemDef __0, GameObject __result)
    {
        if (collecting != null && __result && __result.TryGetComponent<Weenie>(out var unit))
            collecting.drones.Add((unit, __0));
    }

    static Vector3 Origin(FacilitySosig unit) =>
        unit.mode == FacilitySosig.Mode.Spawner ? unit.spawner.transform.position : unit.position;

    void LateUpdate()
    {
        if (!waiting || !owner || !owner.levelGen || !owner.levelGen.DoneGenerating) return;
        // Allow the finale and other scene spawners to finish their first frame.
        if (!ready) { ready = true; return; }
        waiting = false;
        try
        {
            var level = owner.levelGen.level;
            Physics.SyncTransforms();
            foreach (var unit in level.sosigs)
                if (unit.mode != FacilitySosig.Mode.Spawner || unit.spawner) occupied.Add(Origin(unit));
            foreach (var unit in Singleton<AIManager>.I.sosigs)
                if (unit && unit.body && unit.body.coreTarget) occupied.Add(unit.body.coreTarget.position);
            foreach (var drone in UnityEngine.Object.FindObjectsByType<Weenie>(FindObjectsSortMode.None))
                occupied.Add(drone.transform.position);
            // Copy the lists first, because both paths change the level's own list.
            float carry = 0;
            var groups = pending.Where(b => ReferenceEquals(b.level, level)).Select(b => (batch: b,
                units: level.sosigs.GetRange(b.first, System.Math.Min(b.end, level.sosigs.Count) - b.first))).ToList();
            foreach (var (batch, units) in groups)
            {
                try { Adjust(batch, units, ref carry); }
                catch (Exception ex) { log.LogError(ex); }
            }
            log.LogInfo($"Enemies at {enemyPercent}%: {added} added, {removed} removed, {skipped} without space.");
        }
        catch (Exception ex) { log.LogError(ex); }
        finally { pending.Clear(); occupied.Clear(); }
    }

    static readonly FieldInfo spawned = AccessTools.Field(typeof(FacilitySosig), "activeSosig");

    // Carrying the remainder from one enemy to the next keeps the level's total
    // close to the setting, including values such as 150 or 70 percent.
    static int Copies(ref float carry)
    {
        carry += enemyPercent / 100f - 1;
        int whole = (int)System.Math.Truncate(carry + (carry < 0 ? -.001f : .001f));
        carry -= whole;
        return whole;
    }

    static void Adjust(Batch batch, List<FacilitySosig> units, ref float carry)
    {
        for (int i = 0; i < units.Count; i++)
        {
            var original = units[i];
            if (original.mode == FacilitySosig.Mode.Spawner && !original.spawner) { skipped++; continue; }
            var settings = original.mode == FacilitySosig.Mode.Spawner
                ? original.spawner.spawnParams : original.spawnParams;
            if (settings == null || settings.team == AIManager.Team.Friendly || !original.Alive) continue;
            int copies = Copies(ref carry);
            if (copies < 0)
            {
                // A key card may be the only way through this level.
                if (original.profile && original.profile.name.Contains("SecCard")) continue;
                // Leaving the list also stops the game respawning this one.
                batch.level.sosigs.Remove(original);
                if (spawned.GetValue(original) is Sosig body && body) body.DestroySosig();
                removed++;
                continue;
            }
            for (int n = 0; n < copies; n++)
            {
                if (!FindSpace(Origin(original), false, out var position)) { skipped++; continue; }
                var copySettings = settings.Copy();
                copySettings.guardPoint = null;
                copySettings.plinkPoint = null;
                var extra = new FacilitySosig(original.profile, position, copySettings,
                    batch.seed ^ (batch.first + i) ^ 0x4a06318c ^ (n << 20));
                if (!extra.Spawn()) { skipped++; continue; }
                batch.level.sosigs.Add(extra);
                added++;
            }
        }
        foreach (var drone in batch.drones)
        {
            if (!drone.unit || drone.unit.team == AIManager.Team.Friendly) continue;
            int copies = Copies(ref carry);
            if (copies < 0) { UnityEngine.Object.Destroy(drone.unit.gameObject); removed++; continue; }
            var pose = drone.unit.transform;
            for (int n = 0; n < copies; n++)
            {
                if (!FindSpace(pose.position, true, out var position)) { skipped++; continue; }
                var copy = Items.SpawnItem(drone.item, position, pose.rotation);
                if (!copy || !copy.TryGetComponent<Weenie>(out var extra)) { skipped++; continue; }
                extra.team = drone.unit.team;
                added++;
            }
        }
    }

    static bool TooClose(float dx, float dy, float dz) =>
        System.Math.Abs(dy) < 2.25f && dx * dx + dz * dz < 1.5f * 1.5f;

    static bool FindSpace(Vector3 origin, bool flying, out Vector3 position)
    {
        position = default;
        if (!NavMesh.SamplePosition(origin, out var center, 3f, NavMesh.AllAreas)) return false;
        for (int i = 0; i < 48; i++)
        {
            float angle = i * 2.399963f;
            float radius = 1.65f + .08f * i;
            var target = center.position + new Vector3(Mathf.Cos(angle), 0, Mathf.Sin(angle)) * radius;
            if (!NavMesh.SamplePosition(target, out var hit, .6f, NavMesh.AllAreas) ||
                NavMesh.Raycast(center.position, hit.position, out _, NavMesh.AllAreas)) continue;
            var point = hit.position;
            if (flying) point.y += Mathf.Clamp(origin.y - center.position.y, .5f, 2f);
            if (Mathf.Abs(hit.position.y - center.position.y) > .6f) continue;
            if (occupied.Exists(other => TooClose(other.x-point.x, other.y-point.y, other.z-point.z))) continue;
            bool blocked = flying
                ? Physics.CheckSphere(point, .4f, Physics.AllLayers, QueryTriggerInteraction.Ignore)
                : Physics.CheckCapsule(point + Vector3.up * .46f, point + Vector3.up * 1.48f,
                    .38f, Physics.AllLayers, QueryTriggerInteraction.Ignore);
            if (blocked) continue;
            occupied.Add(point);
            position = point;
            return true;
        }
        return false;
    }
}
