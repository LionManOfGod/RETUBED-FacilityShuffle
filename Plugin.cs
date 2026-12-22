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
using Rooms = Footlong.LevelLayoutUtils.EnemyEncounterGroup;
using Patrols = Footlong.LevelLayoutUtils.HallEnemies;

[BepInPlugin(Id, "Facility Shuffle", "1.12.0")]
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
    static int added, skipped;

    void Awake()
    {
        log = Logger;
        hooks = new Harmony(Id);
        hooks.PatchAll(typeof(FacilityShuffle).Assembly);
        log.LogInfo("Facility Shuffle ready.");
    }

    void OnDestroy()
    {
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
        if (!__0 || __0.Occupied || !__1 || __2 == null) return true;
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

    static TierLoot equipment;

    [HarmonyPrefix, HarmonyPatch(typeof(LootPatternDef), nameof(LootPatternDef.GenerateLoot))]
    static bool RollEquipment(LootPatternDef __instance, LootGenerationContext __0)
    {
        if (equipment == null || !equipment.Matches(__instance, __0, out bool ammo)) return true;
        try { equipment.Generate(__0, ammo); }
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
                if (!Eligible(run) || !ReferenceEquals(run.GetCurrentLevel()?.GetLevel()?.layout, __instance)) return;
                int tier = LootTier(run.currentStage.stage);
                string key = "extref://footlong.base/FacilityLootTable/" + lootTables[tier - 1];
                if (!ExternalReference<FacilityLootTableDef>.TryCreate(key, out var id) ||
                    !id.TryGetAsset(out var table))
                {
                    log.LogWarning($"Missing {key}, keeping original loot.");
                    return;
                }
                __2 = new LootBudget { RemainingBudget = table.TotalBudget, BaseBudgetValue = table.BaseBudgetValue };
                __1 = table;
                equipment = new TierLoot(table, tier) { roomTable = table, roomBudget = __2, roomSeed = run.seed };
                log.LogInfo($"Loot tier {tier}: {key}, {equipment}");
            }
            catch (Exception ex) { log.LogError(ex); }
        }
    }

    // Only the four later layouts when shuffled into the opening stage.
    // Preserve the grid, room padding, room counts and connection rules.
    static void CompactOpening(LevelLayoutCreator layout, int stage)
    {
        if (stage != 0 || !(layout is LevelLayoutCreatorLoop ||
            layout is LevelLayoutCreatorLinear2Layer || layout is LevelLayoutCreatorHabs ||
            layout is LevelLayoutCreatorStilts)) return;

        var spacing = layout.GetType().GetField("roomSpacing",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (spacing?.FieldType != typeof(float))
        {
            log.LogWarning("Opening room spacing unavailable. Using default layout.");
            return;
        }
        float original = (float)spacing.GetValue(layout);
        float compact = original * 0.70f;
        restore += () => spacing.SetValue(layout, original);
        spacing.SetValue(layout, compact);
        log.LogInfo($"Stage 1 room spacing: {original} m -> {compact} m.");
    }

    static void ResetStage()
    {
        equipment = null;
        standaloneRooms = null;
        pending.Clear();
        waiting = ready = false;
        bridge = false;
        collecting = null;
        occupied.Clear();
        added = skipped = 0;
        active = null;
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
            string mode = run.config.mode.RefId;
            if (mode != "extref://footlong.base/FacilityGameMode/FGM_Campaign" &&
                mode != "extref://footlong.base/FacilityGameMode/FGM_FreePlay") return;
            var current = run.GetCurrentLevel()?.GetLevel();
            if (!current || current.layout == null || !layouts.Contains(current.layout.GetType())) return;
            owner = __instance;
            bridge = current.layout is LevelLayoutCreatorBunkerFinale;
            waiting = true;
            log.LogInfo($"Preparing extra enemies for {current.displayName}.");
            if (!Eligible(run)) return;
            int stage = run.currentStage.stage;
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
            CompactOpening(map.layout, stage);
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
            foreach (var batch in pending)
            {
                if (!ReferenceEquals(batch.level,level)) continue;
                try { Expand(batch); }
                catch (Exception ex) { log.LogError(ex); }
            }
            if (bridge) AddBridgeGuards(level);
            log.LogInfo($"Extra enemies: {added} added, {skipped} skipped.");
        }
        catch (Exception ex) { log.LogError(ex); }
        finally { pending.Clear(); occupied.Clear(); }
    }

    static void AddBridgeGuards(GeneratedLevel level)
    {
        // The Bridge has a civilian breakroom and no ordinary combat encounters.
        var lounge = level.layout.rooms.FirstOrDefault(r =>
            r.profile && r.profile.RefId.RefId == "extref://footlong.base/Room_Bunker_Finale_Breakroom")?.instance;
        if (!lounge || !ExternalReference.TryCreate("extref://footlong.base/SosigProfilePool/SPP_AlertResponseRanged", out var id)
            || !id.TryGetAsset<SosigProfilePool>(out var pool)) { skipped += 2; return; }
        int count = 0;
        foreach (var marker in lounge.GetComponentsInChildren<SosigSpawner>())
        {
            if (marker.spawnParams == null || !FindSpace(marker.transform.position, false, out var point)) continue;
            if (!level.TryGetRoom(point, out var room) || room != lounge) continue;
            int seed = owner.levelGen.seed ^ (0x4220 + count);
            var profile = pool.GetProfile(seed).GetAsset();
            if (!profile) continue;
            var settings = marker.spawnParams.Copy();
            settings.team = AIManager.Team.Hostile;
            settings.neutralSecurity = false;
            settings.guardPoint = null;
            var guard = new FacilitySosig(profile, point, settings, seed);
            if (!guard.Spawn()) continue;
            level.sosigs.Add(guard);
            added++;
            if (++count == 2) break;
        }
        skipped += 2 - count;
    }

    static void Expand(Batch batch)
    {
        var units = batch.level.sosigs;
        int end = System.Math.Min(batch.end, units.Count);
        for (int i = batch.first; i < end; i++)
        {
            var original = units[i];
            if (original.mode == FacilitySosig.Mode.Spawner && !original.spawner) { skipped++; continue; }
            var settings = original.mode == FacilitySosig.Mode.Spawner
                ? original.spawner.spawnParams : original.spawnParams;
            if (settings == null || settings.team == AIManager.Team.Friendly || !original.Alive) continue;
            if (!FindSpace(Origin(original), false, out var position)) { skipped++; continue; }
            var copySettings = settings.Copy();
            copySettings.guardPoint = null;
            copySettings.plinkPoint = null;
            var extra = new FacilitySosig(original.profile, position, copySettings, batch.seed ^ i ^ 0x4a06318c);
            if (!extra.Spawn()) { skipped++; continue; }
            units.Add(extra);
            added++;
        }
        foreach (var drone in batch.drones)
        {
            if (!drone.unit || drone.unit.team == AIManager.Team.Friendly) continue;
            var pose = drone.unit.transform;
            if (!FindSpace(pose.position, true, out var position)) { skipped++; continue; }
            var copy = Items.SpawnItem(drone.item, position, pose.rotation);
            if (!copy || !copy.TryGetComponent<Weenie>(out var extra)) { skipped++; continue; }
            extra.team = drone.unit.team;
            added++;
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









