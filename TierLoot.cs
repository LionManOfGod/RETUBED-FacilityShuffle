using System;
using System.Collections.Generic;
using System.Linq;
using Footlong.Content;

// Only active for patterns and sources in the current shuffled stage's table.
internal sealed partial class TierLoot
{
    readonly Dictionary<(LootPatternDef, ILootItemSource), bool> rolls =
        new Dictionary<(LootPatternDef, ILootItemSource), bool>();
    readonly List<ItemDef> guns = new List<ItemDef>();
    readonly List<ItemDef> mags = new List<ItemDef>();
    readonly List<ItemDef> rounds = new List<ItemDef>();
    readonly ItemDef box;
    readonly int tier;

    static int Rank(ItemDef item) => GearRanks.Tier(item.RefId.RefId);

    internal TierLoot(FacilityLootTableDef table, int tier)
    {
        this.tier = tier;
        foreach (var entry in table.Entries)
        {
            if (entry.Incidence <= 0 || !(entry.Loot is LootPatternDef pattern)) continue;
            bool ammo = (entry.LootClass & LootClass.Ammunition) != 0;
            if (!ammo && (entry.LootClass & LootClass.Firearm) == 0 &&
                !(entry.LootClass == LootClass.VendO &&
                  pattern.RefId.ObjectPath.StartsWith("LootPattern/LP_FirearmBase_", StringComparison.OrdinalIgnoreCase))) continue;
            if (entry.ItemSource != null) rolls[(pattern, entry.ItemSource)] = ammo;
        }
        box = ExternalReference<ItemDef>.Create("extref://footlong.base/Item/AmmoBox").GetAsset();
        var supportedRounds = new HashSet<RoundTypeDef>();
        var supportedMags = new HashSet<RoundContainerTypeDef>();
        foreach (var item in ItemDb.GetAllItems())
        {
            if (!item.TryGetProperty<ItemLootDef>(out var loot) || Rank(item) == 0 || loot.Incidence <= 0 ||
                !item.TryGetProperty<ItemVendableDef>(out _) ||
                !item.TryGetProperty<ItemSpawnerDef>(out var spawner) || spawner.IsHidden) continue;
            if (item.TryGetProperty<ItemFirearmDef>(out var gun))
            {
                supportedRounds.UnionWith(gun.RoundTypes);
                supportedMags.UnionWith(gun.CompatibleContainers);
                if (Rank(item) == tier) guns.Add(item);
            }
            else if (item.TryGetProperty<ItemRoundContainerDef>(out _) && Rank(item) <= tier) mags.Add(item);
            else if (item.TryGetProperty<ItemRoundDef>(out _) && Rank(item) <= tier) rounds.Add(item);
        }
        rounds.RemoveAll(i => !supportedRounds.Contains(i.GetProperty<ItemRoundDef>().ParentType));
        mags.RemoveAll(i => !supportedMags.Contains(i.GetProperty<ItemRoundContainerDef>().Type));
    }

    internal IEnumerable<ItemDef> BlueprintItems() =>
        guns.Concat(mags.Where(i => Rank(i) == tier)).Concat(rounds.Where(i => Rank(i) == tier));

    public override string ToString() =>
        $"{guns.Count} guns, {mags.Count(i => Rank(i)==tier)} loose magazines, {rounds.Count(i => Rank(i)==tier)} loose rounds";

    internal bool Matches(LootPatternDef pattern, LootGenerationContext ctx, out bool ammo) =>
        rolls.TryGetValue((pattern, ctx.OverrideItemsSource), out ammo);

    static int Cost(ItemDef i) => i.GetProperty<ItemVendableDef>().TotalMaterials;

    internal void Generate(LootGenerationContext ctx, bool ammoOnly)
    {
        int budget = Math.Min(ctx.MaterialBudgetTarget, ctx.MaterialBudgetRemaining);
        ItemDef Pick(IEnumerable<ItemDef> items) =>
            LootUtils.SelectRandomWeighted(items.Where(i => Cost(i) <= budget), ctx.Random);

        ItemDef PickSupply(IEnumerable<ItemDef> items)
        {
            var current = Pick(items.Where(i => Rank(i) == tier));
            if (current != null || ammoOnly) return current;
            return Pick(items.Where(i => Rank(i) < tier));
        }

        ItemFirearmDef gun = null;
        if (!ammoOnly)
        {
            var item = Pick(guns);
            if (item == null) return;
            ctx.AddLootItem(new LootItem(item));
            budget -= Cost(item);
            gun = item.GetProperty<ItemFirearmDef>();
        }

        // Later maps only have SingleMag slots. Split supply rolls so boxes still appear.
        // Keep blanks in loose loot only. Gun bundles should have a usable load.
        var available = rounds.Where(i => ammoOnly ||
            (i.RefId.RefId != "extref://footlong.base/Round_45_70Govt_Blank" &&
             gun.RoundTypes.Contains(i.GetProperty<ItemRoundDef>().ParentType)));
        LootItem supply = null;
        int count = ammoOnly ? 8 : 5;
        if (!ammoOnly || ctx.Random.Next(2) == 0)
        {
            var mag = PickSupply(mags.Where(i => ammoOnly ||
                gun.CompatibleContainers.Contains(i.GetProperty<ItemRoundContainerDef>().Type) &&
                available.Any(r => i.GetProperty<ItemRoundContainerDef>().CompatibleRoundTypes
                    .Contains(r.GetProperty<ItemRoundDef>().ParentType))));
            if (mag != null)
            {
                supply = new LootItem(mag);
                budget -= supply.MaterialCost;
                var container = mag.GetProperty<ItemRoundContainerDef>();
                available = available.Where(r => container.CompatibleRoundTypes.Contains(r.GetProperty<ItemRoundDef>().ParentType));
                count = Math.Max(1, (int)(container.Capacity * ((ammoOnly ? .4 : .2) + ctx.Random.NextDouble() * .3)));
            }
        }
        var round = PickSupply(available);
        if (round != null)
        {
            int cost = Cost(round);
            if (cost > 0) count = Math.Min(count, budget / cost);
            if (supply == null) supply = new LootItem(box) { MaterialCost = 0 };
            supply.FillRound = round.GetProperty<ItemRoundDef>();
            supply.FillRoundCount = count;
            supply.MaterialCost += count * cost;
        }
        if (supply != null) ctx.AddLootItem(supply);
    }
}



