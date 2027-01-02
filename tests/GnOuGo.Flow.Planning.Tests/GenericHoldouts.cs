namespace GnOuGo.Flow.Planning.Tests;

// Frozen before changing the planner. Exercise every length with both independent catalogs.
internal static class GenericHoldouts
{
    internal static readonly int[] Lengths = [1, 5, 10, 20, 50, 100, 250, 500];
    internal static readonly int[] CatalogSeeds = [37813, 79379];
    internal static readonly int[] RepairPositions = [1, 100, 250, 499];
}
