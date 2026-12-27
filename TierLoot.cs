using System;
using System.Collections.Generic;
using System.Linq;
using Footlong.Content;
using HarmonyLib;

// Only active for patterns and sources in the current shuffled stage's table.
internal sealed partial class TierLoot
{
    readonly Dictionary<(LootPatternDef, ILootItemSource), bool> rolls =
        new Dictionary<(LootPatternDef, ILootItemSource), bool>();
    readonly List<ItemDef> guns = new List<ItemDef>();
    readonly List<ItemDef> mags = new List<ItemDef>();
    readonly List<ItemDef> rounds = new List<ItemDef>();
    readonly ItemDef box;
    // The level's number. The list of things is the game's own for that level.
    readonly int tier;
    // Chances of gear tiers 1 to 5 on each level: mostly the level's own guns, and often something better.
    static readonly int[][] Odds = { new[] { 40, 45, 15, 0, 0 }, new[] { 5, 45, 40, 10, 0 }, new[] { 0, 10, 50, 35, 5 }, new[] { 0, 0, 20, 55, 25 }, new[] { 0, 0, 0, 40, 60 } };
    readonly int[] odds;
    readonly int top;

    int Roll(Random random)
    {
        int left = random.Next(100), rank = 0;
        while (rank < 4 && (left -= odds[rank]) >= 0) rank++;
        return rank + 1;
    }

    static int Rank(ItemDef item) => GearRanks.Tier(item.RefId.RefId);

    internal TierLoot(FacilityLootTableDef table, int tier)
    {
        this.tier = tier;
        odds = Odds[Math.Min(tier, 5) - 1];
        top = Array.FindLastIndex(odds, o => o > 0) + 1;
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
                if (odds[Rank(item) - 1] > 0) guns.Add(item);
            }
            else if (item.TryGetProperty<ItemRoundContainerDef>(out _) && Rank(item) <= top) mags.Add(item);
            else if (item.TryGetProperty<ItemRoundDef>(out _) && Rank(item) <= top) rounds.Add(item);
        }
        rounds.RemoveAll(i => !supportedRounds.Contains(i.GetProperty<ItemRoundDef>().ParentType));
        mags.RemoveAll(i => !supportedMags.Contains(i.GetProperty<ItemRoundContainerDef>().Type));
    }

    internal IEnumerable<ItemDef> BlueprintItems() =>
        guns.Concat(mags).Concat(rounds).Where(i => Rank(i) == tier);

    public override string ToString() =>
        $"{guns.Count} guns, {mags.Count} magazines and {rounds.Count} rounds, tiers {string.Join("/", odds)}%";

    internal bool Matches(LootPatternDef pattern, LootGenerationContext ctx, out bool ammo) =>
        rolls.TryGetValue((pattern, ctx.OverrideItemsSource), out ammo);

    static int Cost(ItemDef i) => i.GetProperty<ItemVendableDef>().TotalMaterials;

    // How many magazines or rounds the game gives with a gun in this place, and how full they are.
    static readonly AccessTools.FieldRef<LootPatternDef, int> numMags = AccessTools.FieldRefAccess<LootPatternDef, int>("_numMags");
    static readonly AccessTools.FieldRef<LootPatternDef, int> numRounds = AccessTools.FieldRefAccess<LootPatternDef, int>("_numRounds");
    static readonly AccessTools.FieldRef<LootPatternDef, float> fillMin = AccessTools.FieldRefAccess<LootPatternDef, float>("_magFillMin");
    static readonly AccessTools.FieldRef<LootPatternDef, float> fillMax = AccessTools.FieldRefAccess<LootPatternDef, float>("_magFillMax");
    // Fuller than in the original game.
    const float Fuller = .2f;
    // The guns that lie in this level so far.
    readonly List<ItemDef> placed = new List<ItemDef>();
    internal int Loose, Fitting;

    // False when the game rolls this one itself.
    internal bool Generate(LootPatternDef pattern, LootGenerationContext ctx, bool ammoOnly)
    {
        if (!ammoOnly)
        {
            // What the room cannot pay for becomes the next lower tier.
            for (int rank = Roll(ctx.Random); rank > 0 && !Gun(pattern, ctx, rank); rank--) { }
            return true;
        }
        // Loose magazines and rounds are the game's own. One in three fits a gun of this level instead.
        Loose++;
        if (ctx.Random.Next(3) != 0 || placed.Count == 0) return false;
        var item = placed[ctx.Random.Next(placed.Count)];
        if (!Supply(ctx, item.GetProperty<ItemFirearmDef>(), Rank(item), 1, .6f, 1, 8)) return false;
        Fitting++;
        return true;
    }

    bool Gun(LootPatternDef pattern, LootGenerationContext ctx, int tier)
    {
        int budget = Math.Min(ctx.MaterialBudgetTarget, ctx.MaterialBudgetRemaining);
        var item = LootUtils.SelectRandomWeighted(guns.Where(i => Rank(i) == tier && Cost(i) <= budget), ctx.Random);
        if (item == null) return false;
        ctx.AddLootItem(new LootItem(item));
        placed.Add(item);
        float least = Math.Min(1, Math.Max(.2f, fillMin(pattern)) + Fuller), most = Math.Min(1, Math.Max(.5f, fillMax(pattern)) + Fuller);
        Supply(ctx, item.GetProperty<ItemFirearmDef>(), tier, Math.Max(1, numMags(pattern)), least, most, Math.Max(5, numRounds(pattern)) + 1);
        return true;
    }

    // Magazines for this gun, or loose rounds when it takes none.
    bool Supply(LootGenerationContext ctx, ItemFirearmDef gun, int tier, int most, float least, float full, int loose)
    {
        int Left() => Math.Min(ctx.MaterialBudgetTarget, ctx.MaterialBudgetRemaining);
        ItemDef Pick(IEnumerable<ItemDef> items)
        {
            var list = items.Where(i => Cost(i) <= Left()).ToList();
            return LootUtils.SelectRandomWeighted(list.Where(i => Rank(i) == tier), ctx.Random) ??
                LootUtils.SelectRandomWeighted(list.Where(i => Rank(i) < tier), ctx.Random);
        }
        // Something to shoot, never blanks.
        var available = rounds.Where(i => i.RefId.RefId != "extref://footlong.base/Round_45_70Govt_Blank" &&
            gun.RoundTypes.Contains(i.GetProperty<ItemRoundDef>().ParentType)).ToList();
        var mag = Pick(mags.Where(i => gun.CompatibleContainers.Contains(i.GetProperty<ItemRoundContainerDef>().Type) &&
            available.Any(r => i.GetProperty<ItemRoundContainerDef>().CompatibleRoundTypes.Contains(r.GetProperty<ItemRoundDef>().ParentType))));
        var container = mag ? mag.GetProperty<ItemRoundContainerDef>() : null;
        if (container) available.RemoveAll(r => !container.CompatibleRoundTypes.Contains(r.GetProperty<ItemRoundDef>().ParentType));
        var round = Pick(available);
        bool any = false;
        for (int i = 0; container && i < most; i++)
        {
            if (Cost(mag) > Left()) break;
            var one = new LootItem(mag);
            int budget = Left() - one.MaterialCost, count = 0;
            if (round)
            {
                count = Math.Max(1, (int)(container.Capacity * (least + (full - least) * ctx.Random.NextDouble())));
                if (Cost(round) > 0) count = Math.Min(count, budget / Cost(round));
            }
            if (count > 0)
            {
                one.FillRound = round.GetProperty<ItemRoundDef>();
                one.FillRoundCount = count;
                one.MaterialCost += count * Cost(round);
            }
            ctx.AddLootItem(one);
            any = true;
        }
        if (any || !round) return any;
        if (Cost(round) > 0) loose = Math.Min(loose, Left() / Cost(round));
        // A box holds eight.
        for (; loose > 0; loose -= 8)
        {
            int count = Math.Min(8, loose);
            ctx.AddLootItem(new LootItem(box) { FillRound = round.GetProperty<ItemRoundDef>(), FillRoundCount = count, MaterialCost = count * Cost(round) });
            any = true;
        }
        return any;
    }
}
