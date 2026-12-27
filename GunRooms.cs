using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using Footlong;
using Footlong.Content;
using Footlong.PCG;
using Footlong.ProcGen;
using HarmonyLib;

public sealed partial class FacilityShuffle
{
    // Filter just the list consumed by generic loot. Never remove real rooms
    // from the level, or change shared room profiles, encounters or VendOs.
    [HarmonyTranspiler, HarmonyPatch(typeof(LevelLayoutUtils.GenericLootSpawner), "GetAllLootRooms")]
    static IEnumerable<CodeInstruction> GunRoomFilter(IEnumerable<CodeInstruction> instructions)
    {
        var field = AccessTools.Field(typeof(LevelLayout), "rooms");
        foreach (var op in instructions)
        {
            yield return op;
            if (op.LoadsField(field))
                yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(FacilityShuffle), nameof(StockRooms)));
        }
    }

    static List<RoomPlan> StockRooms(List<RoomPlan> rooms)
    {
        var equipment = standaloneRooms ?? FacilityShuffle.equipment;
        if (Off(Toggles.GunRooms) || equipment == null || !owner) return rooms;
        var special = rooms.Where(r => r.instance && TierLoot.IsGunRoom(r.instance.Profile)).ToList();
        if (special.Count == 0) return rooms;
        var ordinary = new List<RoomPlan>(rooms);
        float total = rooms.Where(r => r.instance && r.instance.Profile && r.instance.GetComponentInChildren<LootPoint>())
                           .Sum(r => r.instance.Profile.lootBudgetWeight);
        var budget = equipment.roomBudget;
        float unit = budget.RemainingBudget / System.Math.Max(1f, total);
        foreach (var room in special)
        {
            var instance = room.instance;
            int share = (int)(unit * instance.Profile.lootBudgetWeight);
            var points = instance.GetComponentsInChildren<LootPoint>().Where(p => p.Type == LootPointType.Loot).ToArray();
            try
            {
                int seed = unchecked(equipment.roomSeed ^ (room.position.x * 73856093) ^
                    (room.position.y * 19349663) ^ (room.verticalPosition * 83492791));
                var gun = equipment.StockGunRoom(points, new Random(seed), share);
                if (!gun)
                {
                    log.LogWarning($"No gun fit in {instance.name}, retaining normal loot.");
                    continue;
                }
                log.LogInfo($"Gun room {instance.name}: {gun.RefId.ObjectPath}, {points.Sum(p => p.GetItemCount())} items.");
            }
            catch (Exception ex)
            {
                log.LogError(ex);
                if (!points.Any(p => p.GetItemCount() > 0)) continue;
            }
            ordinary.Remove(room);
            // Guarantee the core kit even when its value exceeds the room share.
            budget.RemainingBudget = System.Math.Max(0, budget.RemainingBudget - share);
            foreach (var p in points) if (p.GetItemCount() > 0) p.SpawnLoot();
        }
        return ordinary;
    }
}

internal sealed partial class TierLoot
{
    internal FacilityLootTableDef roomTable;
    internal LootBudget roomBudget;
    internal int roomSeed;
    static readonly HashSet<string> gunRooms = new HashSet<string> {
        "extref://footlong.base/Room_Bunker_Supply_SecOffice",
        "extref://footlong.base/Room_Bunker_Supply_SecOfficeB",
        "extref://footlong.base/Room_Bunker_Supply_SecOfficeC",
        "extref://footlong.base/Room_Bunker_Supply_Microrange",
        "extref://footlong.base/Room_Bunker_Supply_Gunsmith"
    };

    internal static bool IsGunRoom(RoomProfile p) => p && gunRooms.Contains(p.RefId.RefId);

    internal ItemDef StockGunRoom(LootPoint[] points, Random random, int share)
    {
        bool Place(LootItem item, LootClass category)
        {
            foreach (var p in points.Where(p => p.lootClass == LootClass.Any || (p.lootClass & category) != 0)
                                    .OrderByDescending(p => p.lootClass == category)
                                    .ThenBy(p => p.GetItemCount()).ThenByDescending(p => p.size.x * p.size.y))
                if (p.TryAddLootItem(item)) return true;
            return false;
        }

        int rank = Roll(random);
        var candidates = guns.Where(g => Rank(g) == rank).ToList();
        ItemDef chosen = null;
        while (candidates.Count != 0)
        {
            var pick = LootUtils.SelectRandomWeighted(candidates, random) ?? candidates[0];
            if (Place(new LootItem(pick), LootClass.Firearm)) { chosen = pick; break; }
            candidates.Remove(pick);
        }
        // If the packer rejects every candidate, use the empty gun display
        // directly. All five prefab displays fit every current tier firearm.
        if (!chosen)
        {
            var display = points.FirstOrDefault(p => p.lootClass == LootClass.Firearm && p.GetItemCount() == 0);
            if (!display || guns.Count == 0) return null;
            var usual = guns.Where(g => Rank(g) == rank).ToList();
            chosen = (usual.Count > 0 ? usual : guns)[random.Next((usual.Count > 0 ? usual : guns).Count)];
            var bounds = chosen.Bounds;
            var up = chosen.SpawnUpAxis.AsRotation();
            var size = up * bounds.size;
            if (System.Math.Abs(size.z) > System.Math.Abs(size.x))
                up = UnityEngine.Quaternion.AngleAxis(-90f, UnityEngine.Vector3.up) * up;
            var rotation = display.transform.rotation * up;
            var center = display.transform.position + display.transform.up * (System.Math.Abs(size.y) * .5f + .015f);
            if (!LootSpawning.SpawnLootItem(new LootItem(chosen), center - rotation * bounds.center, rotation))
                return null;
        }
        placed.Add(chosen);
        share -= Cost(chosen);
        var gun = chosen.GetProperty<ItemFirearmDef>();
        var types = gun.RoundTypes;
        var containers = gun.CompatibleContainers;
        var loads = rounds.Where(r => !r.RefId.RefId.EndsWith("_Blank", StringComparison.Ordinal) &&
            types.Contains(r.GetProperty<ItemRoundDef>().ParentType)).ToList();
        var compatible = mags.Where(m => {
            var def = m.GetProperty<ItemRoundContainerDef>();
            return containers.Contains(def.Type) && loads.Any(r =>
                def.CompatibleRoundTypes.Contains(r.GetProperty<ItemRoundDef>().ParentType));
        }).ToList();

        ItemDef Pick(List<ItemDef> list) => list.Count == 0 ? null :
            (LootUtils.SelectRandomWeighted(list, random) ?? list[0]);
        var mag = Pick(compatible);
        var magDef = mag ? mag.GetProperty<ItemRoundContainerDef>() : null;
        if (magDef) loads.RemoveAll(r => !magDef.CompatibleRoundTypes.Contains(r.GetProperty<ItemRoundDef>().ParentType));
        var ammo = Pick(loads);
        if (!ammo) return chosen;
        var round = ammo.GetProperty<ItemRoundDef>();
        bool AddSupply(bool useMag, bool required)
        {
            var supply = new LootItem(useMag ? mag : box);
            supply.FillRound = round;
            supply.FillRoundCount = useMag ? System.Math.Max(1, (int)System.Math.Ceiling(magDef.Capacity * .5)) : 8;
            supply.MaterialCost = (useMag ? Cost(mag) : 0) + Cost(ammo) * supply.FillRoundCount;
            if (!required && supply.MaterialCost > share) return false;
            if (!Place(supply, LootClass.Ammunition)) return false;
            share -= supply.MaterialCost;
            return true;
        }
        bool hasMag = mag && AddSupply(true, true);
        AddSupply(false, !hasMag);

        if (share > 0 && chosen.TryGetProperty<ItemMountDef>(out var mounts))
        {
            var direct = mounts.MountsOnThis.Where(m => m).ToArray();
            var options = roomTable.Entries.Where(e => e.Incidence > 0 && (e.LootClass & LootClass.Attachment) != 0)
                .Select(e => e.ItemSource).OfType<ItemFilterDef>().SelectMany(f => f.GetFilteredItems())
                .Where(i => i && i.TryGetProperty<ItemAttachmentDef>(out var a) &&
                    a.MountTypes.Any(m => direct.Contains(m)) && i.TryGetProperty<ItemVendableDef>(out _) &&
                    Cost(i) <= share && i.TryGetProperty<ItemLootDef>(out var loot) && loot.Incidence > 0 &&
                    i.TryGetProperty<ItemSpawnerDef>(out var spawner) && !spawner.IsHidden).Distinct().ToList();
            var attachment = Pick(options);
            if (attachment && Place(new LootItem(attachment), LootClass.Attachment)) share -= Cost(attachment);
        }
        if (share > 0) AddSupply(hasMag, false);
        return chosen;
    }
}



