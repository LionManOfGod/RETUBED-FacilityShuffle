using System;
using System.Collections.Generic;
using System.Linq;
using Footlong;
using Footlong.Content;
using Footlong.PCG;
using Footlong.ProcGen;
using HarmonyLib;
using UnityEngine;

public sealed partial class FacilityShuffle
{
    static TierLoot standaloneRooms;

    // After layout modifiers, before the grid is consumed and prefabs loaded.
    [HarmonyPrefix, HarmonyPatch(typeof(GeneratedLevel), MethodType.Constructor,
        new Type[] { typeof(LevelProfile), typeof(LevelLayout) })]
    static void EnsureGunRoom(LevelLayout __1)
    {
        if (Off(Toggles.GunRooms) || !owner || !waiting || __1?.rooms == null) return;
        try
        {
            var layout = __1;
            if (layout.rooms.Any(r => TierLoot.IsGunRoom(r.profile)))
            {
                log.LogInfo("Gun room already present. Keeping original layout.");
                return;
            }
            var pool = ExternalReference<RoomPool>.Create("extref://footlong.base/RoomPool_Bunker Supply").GetAsset();
            var supplies = pool.rooms.Select(r => r.GetAsset()).Where(r => r).ToList();
            var choices = supplies.Where(TierLoot.IsGunRoom).ToList();
            var rng = new System.Random(Facility.Run.GetCurrentLevelSeed() ^ 0x44128f1);
            var selected = choices[rng.Next(choices.Count)];
            // All bunker supplies have a single identically aligned entrance.
            // Prefer an exact footprint. A deep pit can also be replaced by a
            // shallower room while retaining its original reserved clearance.
            var candidates = layout.rooms.Where(r => supplies.Contains(r.profile) &&
                r.profile.entrances.Length == 1 && r.entrancesOpen[0] &&
                r.GetEntranceCoord(r.profile.entrances[0]) == r.GetEntranceCoord(selected.entrances[0]) &&
                r.profile.entrances[0].verticalPosition == selected.entrances[0].verticalPosition)
                .OrderBy(r => r.profile.gridSize == selected.gridSize ? 0 : 1).ToList();
            if (candidates.Count > 0)
            {
                var slot = candidates[0];
                log.LogInfo($"Gun room: replacing {slot.profile.name} with {selected.name}.");
                slot.profile = selected;
                return;
            }

            // The Bridge finale has no supply slots. Also handle regular maps
            // where the generator failed every supply-room placement.
            HallwayTileset tiles = null;
            foreach (var layer in layout.layers)
            {
                var halls = layer.grid.AllCoords().Where(p => layer.grid.ReadCell(p).value == GridValue.Hallway)
                    .OrderBy(p => rng.Next()).ToArray();
                var one = new List<Vector2Int>(1);
                foreach (var point in halls)
                {
                    if (!tiles) tiles = layer.grid.ReadCell(point).hallTileset;
                    one.Clear();
                    one.Add(point);
                    if (!LevelLayoutUtils.TryPlaceSideRoom(one, layout, layer, selected, true,
                            rng.Next(), out var placed) || placed == null) continue;
                    layout.rooms.Add(placed);
                    log.LogInfo($"Gun room: attached {selected.name} to existing hallway.");
                    return;
                }
            }
            if (tiles && LevelLayoutUtils.InjectRoom(selected, tiles, layout, rng.Next()) != null)
                log.LogInfo($"Gun room: added {selected.name} with connecting hallway.");
            else log.LogWarning("Gun room: no safe placement found.");
        }
        catch (Exception ex) { log.LogError(ex); }
    }

    // Single-level selection uses the map's native tier. The finale has no
    // generic loot pass, so run the gun-room-only pass there at the tier cap.
    [HarmonyPatch]
    static class AdditionalRoomLoot
    {
        static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            foreach (var layout in layouts)
                yield return AccessTools.DeclaredMethod(layout, nameof(LevelLayoutCreator.PostGenerateLevel));
        }

        static void Prefix(LevelLayoutCreator __instance, GeneratedLevel __0, LootBudget __2)
        {
            var run = Facility.Run;
            // Without tiered loot, a run also uses each map's native tier here.
            if (Off(Toggles.GunRooms) || !owner || !waiting || run == null ||
                (!bridge && Eligible(run) && !Off(Toggles.Loot))) return;
            try
            {
                if (!ReferenceEquals(run.GetCurrentLevel()?.GetLevel()?.layout, __instance)) return;
                int tier = LootTier(Array.IndexOf(layouts, __instance.GetType()));
                var table = ExternalReference<FacilityLootTableDef>.Create(
                    "extref://footlong.base/FacilityLootTable/" + lootTables[tier - 1]).GetAsset();
                standaloneRooms = new TierLoot(table, tier) {
                    roomTable = table, roomSeed = run.GetCurrentLevelSeed(),
                    roomBudget = bridge ? new LootBudget { RemainingBudget = table.BaseBudgetValue } : __2
                };
                if (bridge) StockRooms(__0.layout.rooms);
            }
            catch (Exception ex) { log.LogError(ex); }
        }
    }
}
