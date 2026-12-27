using System;
using System.Collections.Generic;
using Footlong.Content;

// How often each kind of hostile appears in the places where the game puts it.
// This comes on top of the level's own enemy setting.
public sealed partial class FacilityShuffle
{
    const int Drones = 9;
    static readonly (string profile, string label)[] kinds = {
        ("SProfile_SoSecGuard", "SoSec guards"), ("SProfile_SoSecEnforcer", "SoSec enforcers"),
        ("SProfile_OperatorGuard", "Response officers"), ("SProfile_Greydog_Basic_Melee", "Greydogs"),
        ("SProfile_Greydog_Mini", "Mini greydogs"), ("SProfile_Greydog_Fast", "Fast greydogs"),
        ("SProfile_Greydog_Exploding", "Exploding greydogs"), ("SProfile_Greydog_Basic_Grenadier", "Greydog grenadiers"),
        ("SProfile_Greydog_Heavy", "Heavy greydogs"), (null, "Drones")
    };
    static readonly StageControl[] npcs = new StageControl[kinds.Length];

    void BindNpcs()
    {
        for (int i = 0; i < kinds.Length; ++i)
            npcs[i] = Bind("NPC spawn chance", kinds[i].label, "Shuffle: NPCs", kinds[i].label + " (%)", 0, 300, 100, Snap,
                "100 is the usual chance in the levels where this kind appears. 0 removes it.");
    }

    static int KindOf(SosigProfile profile) =>
        profile ? Array.FindIndex(kinds, k => k.profile != null && profile.name.StartsWith(k.profile, StringComparison.Ordinal)) : -1;

    // A kind left at 100 shares one running remainder, so the level's total stays
    // close to its setting. Any other kind starts at a random point, which makes
    // 50 percent of a single enemy a real one in two chance and 0 always none.
    static readonly Dictionary<int, float> chances = new Dictionary<int, float>();
    static int Copies(int kind, ref float carry)
    {
        int chance = kind < 0 || !On ? 100 : Snap(npcs[kind].setting.Value);
        if (chance == 100) return Copies(ref carry);
        if (!chances.TryGetValue(kind, out float start)) start = UnityEngine.Random.value;
        float sum = start + enemyPercent * chance / 10000f;
        int whole = (int)Math.Floor(sum + .0001f);
        chances[kind] = Math.Max(0, sum - whole);
        return whole - 1;
    }
}
