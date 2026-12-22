using System;

internal static class Route
{
    // Each entry gives the original stage supplying the map at this position.
    internal static int[] Order(int seed) => Shuffle(seed, new[] { 0, 1, 2, 3, 4 });

    // Runs saved by 1.0 kept Warehouses in the third slot.
    internal static int[] LegacyOrder(int seed) => Shuffle(seed, new[] { 0, 1, 3, 4 });

    static int[] Shuffle(int seed, int[] movable)
    {
        var rng = new Random(seed ^ 0x53a7162d);
        int[] order = { 0, 1, 2, 3, 4, 5 };
        do
        {
            for (int i = movable.Length - 1; i > 0; --i)
            {
                int a = movable[i];
                int b = movable[rng.Next(i + 1)];
                (order[a], order[b]) = (order[b], order[a]);
            }
        } while (Array.TrueForAll(movable, i => order[i] == i));
        return order;
    }
}
